import { useEffect, useRef, useState, type ReactElement } from 'react';
import type { ApiClient } from '../api/client';
import { LookupWidget, MultiLookupWidget } from '../widgets';
import type { LookupOption } from '../widgets/types';

/**
 * A reference filter of the list filter bar (spec filter-pickers section 4): a picker over the filter's lookup whose
 * chosen option's id is the filter's value. It shows the chosen record's name, resolved from the lookup when it only has
 * the id (a reload: FP33); the name itself is never reported, stored or logged (FP50).
 */
export interface ReferenceFilterProps {
  /** DOM id of the input. */
  id: string;
  /** The filter's parameter name, e.g. `customerId`. */
  field: string;
  /** Visible label, localized: the filter column's label (*Customer* / *Klient*). */
  label: string;
  /** The lookup entity it searches, e.g. `customer` (`GET /lookup/customer`). */
  entity: string;
  /** The chosen id, or '' when nothing is chosen. */
  value: string;
  /** Called with the chosen option's id, or '' when the person clears the box. */
  onChange: (id: string) => void;
  client: ApiClient;
  companyId: string;
}

/**
 * The picker of a reference filter. Typing searches the lookup as forms do (the shared lookup widget); a pick reports the
 * option's id and shows its name at once. A value that arrives from outside (the address after a reload, Back) is shown by
 * asking the lookup once with the id as text and taking the option whose id equals it (spec open question 5); when the
 * lookup does not offer it, the box shows the id (FP34). An answer for a value no longer chosen is dropped.
 */
export function ReferenceFilter({ id, field, label, entity, value, onChange, client, companyId }: ReferenceFilterProps): ReactElement {
  // What the box shows for the current value: the picked or resolved option, or null while nothing is chosen.
  const [shown, setShown] = useState<LookupOption | null>(null);
  const shownRef = useRef<LookupOption | null>(null);
  const valueRef = useRef(value);
  valueRef.current = value;
  // The name being asked for: one request per value, even when the effect runs again. Each request is its own ticket, so
  // a late answer for a value that was left (and maybe came back) is never shown.
  const resolving = useRef<{ key: string } | null>(null);

  const show = (option: LookupOption | null) => {
    shownRef.current = option;
    setShown(option);
  };

  useEffect(() => {
    const key = JSON.stringify([entity, companyId, value]);
    // The value moved away from the one being asked for: forget that request, so coming back asks again (FP33).
    if (resolving.current && resolving.current.key !== key) resolving.current = null;
    if (value === '') {
      if (shownRef.current !== null) show(null);
      return;
    }

    if (shownRef.current?.id === value) return; // picked here, or already resolved
    if (resolving.current) return; // asked already for this value
    const ticket = { key };
    resolving.current = ticket;
    show(null);
    const settle = (option: LookupOption) => {
      if (resolving.current !== ticket) return; // a late answer: the value was left meanwhile
      resolving.current = null;
      if (valueRef.current === value) show(option);
    };
    client.lookup(entity, value, companyId).then(
      (options) => settle(options.find((o) => o.id === value) ?? { id: value, label: value }),
      () => settle({ id: value, label: value }),
    );
  }, [value, entity, companyId, client]);

  return (
    <div className="list-filter list-picker" data-filter={field}>
      <LookupWidget
        id={id}
        label={label}
        value={shown}
        search={(text) => client.lookup(entity, text, companyId)}
        searchKey={`${entity}\u0000${companyId}`}
        onChange={(option) => {
          show(option);
          onChange(option ? option.id : '');
        }}
      />
    </div>
  );
}

/** The values of a multi-value filter parameter: comma-separated, trimmed, without empties or repeats. */
export function multiValues(value: string): string[] {
  return [...new Set(value.split(',').map((v) => v.trim()).filter((v) => v !== ''))];
}

/**
 * A reference filter that takes several values (spec filter-pickers section 7, FP71-FP74): each pick adds the option's id
 * as a tag of the shared multi-value picker (`MultiLookupWidget`), sent as one comma-separated parameter; a value already
 * chosen adds nothing. A tag shows the option's label and a button named "Remove {label}" (erratum PE14). Values that arrive from outside (a reload) are sent at once and
 * their labels asked from the lookup once each; a value the lookup does not offer shows itself (FP73).
 */
export function MultiReferenceFilter({ id, field, label, entity, value, onChange, client, companyId }: ReferenceFilterProps): ReactElement {
  const values = multiValues(value);
  // The label of each value, by id: from the pick, or resolved from the lookup.
  const [labels, setLabels] = useState<Record<string, string>>({});
  // The values asked for (with their lookup and company), so each is asked once.
  const asked = useRef(new Set<string>());
  const scope = `${entity}\u0000${companyId}`;
  const scopeRef = useRef(scope);
  if (scopeRef.current !== scope) {
    scopeRef.current = scope;
    asked.current = new Set();
  }

  const valuesKey = values.join(',');
  useEffect(() => {
    for (const id of multiValues(valuesKey)) {
      const key = `${scope}\u0000${id}`;
      if (asked.current.has(key)) continue;
      asked.current.add(key);
      const settle = (shown: string) => {
        if (scopeRef.current === scope) setLabels((known) => (known[id] === undefined ? { ...known, [id]: shown } : known));
      };
      client.lookup(entity, id, companyId).then(
        (options) => settle(options.find((o) => o.id === id)?.label ?? id),
        () => settle(id),
      );
    }
  }, [valuesKey, scope, entity, companyId, client]);

  return (
    <div className="list-filter list-picker list-multi" data-filter={field}>
      <MultiLookupWidget
        id={id}
        label={label}
        value={values.map((v) => ({ id: v, label: labels[v] ?? v }))}
        search={(text) => client.lookup(entity, text, companyId)}
        searchKey={scope}
        onChange={(options) => {
          // A new pick is labelled by its option at once; the values already chosen keep theirs (or their pending lookup).
          const picked = options.filter((o) => !values.includes(o.id));
          for (const option of picked) asked.current.add(`${scope}\u0000${option.id}`);
          if (picked.length > 0) setLabels((known) => ({ ...known, ...Object.fromEntries(picked.map((o) => [o.id, o.label])) }));
          onChange(options.map((o) => o.id).join(','));
        }}
      />
    </div>
  );
}
