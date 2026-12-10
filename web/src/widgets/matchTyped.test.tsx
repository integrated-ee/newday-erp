import { useState } from 'react';
import { screen, waitFor } from '@testing-library/react';
import { describedByText } from '../test/fixtures';
import { renderIn } from '../test/render';
import { LookupWidget } from './index';
import { matchTyped } from './LookupWidget';
import type { LookupOption } from './types';

// The typed-code rule of the pickers (#236, spec form-usability F6–F11, decision 5): exact label or id in any
// case, else the only label starting with the text; several = no match ("ambiguous").

const options: LookupOption[] = [
  { id: 'c-1', label: 'Acme OÜ' },
  { id: 'c-2', label: 'Acorn AS' },
  { id: 'EU', label: 'EU' },
  { id: 'EU-SERVICES', label: 'EU-SERVICES' },
  { id: 'X-9', label: 'Põhja Puit OÜ' },
];

describe('matchTyped', () => {
  it.each([
    ['eu', 'EU', 'an exact label wins over a longer one starting with it'],
    ['x-9', 'X-9', 'an exact id, any case'],
    ['acm', 'c-1', 'the only label starting with the text'],
    ['  põhja ', 'X-9', 'surrounding spaces do not count'],
  ])('"%s" is %s (%s)', (typed, id) => {
    const match = matchTyped(typed, options);
    expect(match !== null && match !== 'ambiguous' ? match.id : match).toBe(id);
  });

  it.each([['ac'], ['A']])('"%s" starts several labels: ambiguous, never the first', (typed) => {
    expect(matchTyped(typed, options)).toBe('ambiguous');
  });

  it.each([[''], ['   '], ['zzz'], ['cme']])('"%s" matches nothing', (typed) => {
    expect(matchTyped(typed, options)).toBeNull();
  });

  it('property: a match is always an option whose label or id equals the text, or whose label is the only one starting with it', () => {
    const labels = ['AB', 'ABC', 'ABD', 'B', 'BA', 'C1', 'c2', 'Õun', 'ÕUNAD'];
    const pool: LookupOption[] = labels.map((label, i) => ({ id: `id-${i}`, label }));
    const texts = ['a', 'ab', 'abc', 'b', 'ba', 'c', 'c1', 'C2', 'õ', 'õun', 'id-3', 'x', ''];
    for (let mask = 1; mask < 1 << pool.length; mask += 7) {
      const subset = pool.filter((_, i) => mask & (1 << i));
      for (const text of texts) {
        const match = matchTyped(text, subset);
        const lower = text.trim().toLowerCase();
        const exact = subset.filter((o) => o.label.toLowerCase() === lower || o.id.toLowerCase() === lower);
        const prefixed = subset.filter((o) => o.label.toLowerCase().startsWith(lower));
        if (lower === '') expect(match).toBeNull();
        else if (exact.length > 0) expect(exact).toContain(match);
        else if (prefixed.length === 1) expect(match).toBe(prefixed[0]);
        else expect(match).toBe(prefixed.length > 1 ? 'ambiguous' : null);
      }
    }
  });
});

describe('LookupWidget: an ambiguous code says so (decision 5)', () => {
  function Picker() {
    const [value, setValue] = useState<LookupOption | null>(null);
    return (
      <>
        <LookupWidget id="c" label="Customer" value={value} onChange={setValue} search={async (q) => options.filter((o) => o.label.toLowerCase().includes(q.toLowerCase()))} />
        <input aria-label="Next" />
      </>
    );
  }

  it.each([
    ['en', 'Customer', 'More than one match for “Ac”'],
    ['et', 'Customer', '„Ac” sobib mitmele'],
  ] as const)('%s: "Ac" + Tab keeps the text and marks it', async (locale, label, message) => {
    const { user } = renderIn(<Picker />, locale);
    const field = screen.getByRole('combobox', { name: new RegExp(`^${label}`) });
    await user.type(field, 'Ac');
    await user.tab();
    await waitFor(() => expect(field).toHaveAttribute('aria-invalid', 'true'));
    expect(field).toHaveValue('Ac');
    expect(describedByText(field)).toContain(message);
  });
});
