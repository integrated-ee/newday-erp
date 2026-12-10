import * as Dialog from '@radix-ui/react-dialog';
import { IconSearch } from '@tabler/icons-react';
import { useEffect, useMemo, useState, type KeyboardEvent } from 'react';
import { useI18n, type MessageKey } from '../i18n';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { useReturnFocus } from '../widgets/useReturnFocus';
import { searchPalette, type PaletteItem } from './paletteSearch';

/** A palette entry with what it does. */
export interface PaletteAction extends PaletteItem {
  run: () => void;
}

const MAX_RESULTS = 50;

/**
 * The command palette (Ctrl+K): structured search over commands, views, companies and settings,
 * no AI. Arrow keys move, Enter runs, Escape closes.
 */
export function CommandPalette({ open, onOpenChange, actions }: { open: boolean; onOpenChange: (open: boolean) => void; actions: readonly PaletteAction[] }) {
  const { t, text, locale } = useI18n();
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  // Escape gives the cursor back to the field it was in (F31).
  const returnFocus = useReturnFocus(open);

  const results = useMemo(() => searchPalette(actions, query, locale).slice(0, MAX_RESULTS) as PaletteAction[], [actions, query, locale]);

  useEffect(() => {
    if (!open) setQuery('');
  }, [open]);
  useEffect(() => setActive(0), [query, open]);

  const run = (action: PaletteAction | undefined) => {
    if (!action) return;
    onOpenChange(false);
    action.run();
  };

  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      setActive((i) => Math.min(i + 1, results.length - 1));
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      setActive((i) => Math.max(i - 1, 0));
    } else if (e.key === 'Enter') {
      e.preventDefault();
      run(results[active]);
    }
  };

  const listId = 'palette-results';
  const activeId = results[active] ? `palette-option-${active}` : undefined;

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className="palette" aria-describedby={undefined} onCloseAutoFocus={returnFocus}>
          <Dialog.Title className="visually-hidden">{t('palette.title')}</Dialog.Title>
          <div className="palette-input-row">
            <IconSearch size={16} stroke={1.75} aria-hidden="true" className="palette-icon" />
            <input
              {...NO_AUTOFILL}
              className="palette-input"
              role="combobox"
              aria-expanded="true"
              aria-controls={listId}
              aria-activedescendant={activeId}
              aria-autocomplete="list"
              aria-label={t('palette.placeholder')}
              placeholder={t('palette.placeholder')}
              value={query}
              autoFocus
              onChange={(e) => setQuery(e.target.value)}
              onKeyDown={onKeyDown}
            />
          </div>
          <ul id={listId} role="listbox" className="palette-list" aria-label={t('palette.title')}>
            {results.length === 0 && <li className="palette-empty">{t('palette.noResults')}</li>}
            {results.map((action, index) => (
              <li
                key={action.id}
                id={`palette-option-${index}`}
                role="option"
                aria-selected={index === active}
                className="palette-option"
                onMouseMove={() => setActive(index)}
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => run(action)}
              >
                <span className="palette-kind">{t(`palette.kind.${action.kind}` as MessageKey)}</span>
                <span className="palette-label">{text(action.label)}</span>
                {action.detail && <span className="palette-detail">{action.detail}</span>}
              </li>
            ))}
          </ul>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
