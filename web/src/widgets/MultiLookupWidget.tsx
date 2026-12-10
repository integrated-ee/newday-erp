import { IconX } from '@tabler/icons-react';
import { useI18n } from '../i18n';
import { LookupWidget } from './LookupWidget';
import type { LookupOption, MultiLookupWidgetProps } from './types';

/** A picked value as an option: a lookup option as it is, a plain id with the id as its label. */
const asOption = (value: LookupOption | string): LookupOption => (typeof value === 'string' ? { id: value, label: value } : value);

/**
 * Picks several records (a contract array of ids with a reference, e.g. a count's counters). The picked ones show as
 * tags, each with a remove button, in the order picked; the picker under them adds one more. A record already picked is
 * not added twice. The field's errors (also those on one pick, `countedBy[1]`) show on the picker.
 */
export function MultiLookupWidget({ value, onChange, ...lookup }: MultiLookupWidgetProps) {
  const { t } = useI18n();
  const picked = value.map(asOption);
  const add = (option: LookupOption | null) => {
    if (!option || picked.some((p) => p.id === option.id)) return;
    onChange([...picked, option]);
  };
  const remove = (id: string) => onChange(picked.filter((p) => p.id !== id));
  return (
    <div className="multi-lookup">
      {picked.length > 0 && (
        <ul className="multi-lookup-picked" aria-label={lookup.label}>
          {picked.map((option) => (
            <li key={option.id}>
              <span className="tag">
                {option.label || option.id}
                {!lookup.readOnly && (
                  <button type="button" className="multi-lookup-remove" aria-label={t('lookup.remove', { label: option.label || option.id })} onClick={() => remove(option.id)}>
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
