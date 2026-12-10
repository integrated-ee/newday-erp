import { useEffect, useState } from 'react';
import { LookupWidget, type LookupOption } from '../widgets';
import type { LookupWidgetProps } from '../widgets/types';

export type ExactLookupProps = Omit<LookupWidgetProps, 'value'> & {
  /** A picked option, or a plain prefilled value (a line number as text or number). */
  value: unknown;
  /**
   * Every option of the lookup's scope (its filters, no text, a limit above the default page), shared by the rows of
   * one scope: the prefilled value is found among them, so a line past the first page of the lookup still resolves.
   */
  options: () => Promise<LookupOption[]>;
};

/**
 * A picker whose prefilled plain value is shown as the option whose id equals it exactly (docs/specs/production-web.md
 * mechanism 6, PW116): the lookup is asked with its filters and no text (every option of one order), never with the
 * value as search text, which would also match 10 and 11 for 1. With no such option the value is shown as typed.
 */
export function ExactLookup({ value, search, options, blocked, searchKey, ...rest }: ExactLookupProps) {
  const plain = typeof value === 'string' || typeof value === 'number' ? String(value) : '';
  const [resolved, setResolved] = useState<LookupOption | null>(null);

  useEffect(() => {
    setResolved(null);
    if (plain === '' || blocked !== undefined) return;
    let live = true;
    options().then(
      (all) => {
        if (live) setResolved(all.find((o) => o.id === plain) ?? null);
      },
      () => {},
    );
    return () => {
      live = false;
    };
    // `options` is rebuilt on every render; the lookup's scope is `searchKey`.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [plain, blocked, searchKey]);

  const shown: LookupOption | null =
    value && typeof value === 'object' ? (value as LookupOption) : plain === '' ? null : resolved?.id === plain ? resolved : { id: plain, label: plain };
  return <LookupWidget {...rest} value={shown} search={search} {...(blocked !== undefined ? { blocked } : {})} {...(searchKey !== undefined ? { searchKey } : {})} />;
}
