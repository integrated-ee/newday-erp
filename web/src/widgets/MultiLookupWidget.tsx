import { IconX } from '@tabler/icons-react';
import { useLayoutEffect, useRef } from 'react';
import { useI18n } from '../i18n';
import { LookupWidget } from './LookupWidget';
import type { LookupOption, MultiLookupWidgetProps } from './types';

/** A picked value as an option: a lookup option as it is, a plain id with the id as its label. */
const asOption = (value: LookupOption | string): LookupOption => (typeof value === 'string' ? { id: value, label: value } : value);

/**
 * Picks several records (a contract array of ids with a reference, e.g. a count's counters). The picked ones show as
 * tags, each with a remove button, in the order picked; the picker under them adds one more. A record already picked is
 * not added twice. The field's errors (also those on one pick, `countedBy[1]`) show on the picker. Removing a tag moves the
 * focus to the tag after it, or to the picker when it was the last (#474), so the keyboard never loses its place.
 */
export function MultiLookupWidget({ value, onChange, ...lookup }: MultiLookupWidgetProps) {
  const { t } = useI18n();
  const picked = value.map(asOption);
  const add = (option: LookupOption | null) => {
    if (!option || picked.some((p) => p.id === option.id)) return;
    onChange([...picked, option]);
  };
  const buttons = useRef(new Map<string, HTMLButtonElement>());
  /** After a removal: the removed tag and where the focus goes once it is gone (the next tag's id, or null: the picker). */
  const refocus = useRef<{ removed: string; next: string | null } | null>(null);
  const remove = (id: string) => {
    const at = picked.findIndex((p) => p.id === id);
    refocus.current = { removed: id, next: picked[at + 1]?.id ?? null };
    onChange(picked.filter((p) => p.id !== id));
  };
  // The owner renders the shorter list when it takes the change, maybe later: the focus moves once the tag is gone.
  useLayoutEffect(() => {
    const pending = refocus.current;
    if (pending === null || picked.some((p) => p.id === pending.removed)) return;
    refocus.current = null;
    const target = pending.next === null ? document.getElementById(lookup.id) : buttons.current.get(pending.next);
    target?.focus();
  });
  return (
    <div className="multi-lookup">
      {picked.length > 0 && (
        <ul className="multi-lookup-picked" aria-label={lookup.label}>
          {picked.map((option) => (
            <li key={option.id}>
              <span className="tag">
                {option.label || option.id}
                {!lookup.readOnly && (
                  <button
                    ref={(element) => {
                      if (element) buttons.current.set(option.id, element);
                      else buttons.current.delete(option.id);
                    }}
                    type="button"
                    className="multi-lookup-remove"
                    aria-label={t('lookup.remove', { label: option.label || option.id })}
                    onClick={() => remove(option.id)}
                  >
                    <IconX size={12} aria-hidden="true" />
                  </button>
                )}
              </span>
            </li>
          ))}
        </ul>
      )}
      <LookupWidget {...lookup} required={lookup.required && picked.length === 0} value={null} onChange={add} />
    </div>
  );
}
