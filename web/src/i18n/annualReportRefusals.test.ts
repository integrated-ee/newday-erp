import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { TypedError } from '../contracts/types';
import { localizeError } from './serverText';

// docs/specs/annual-report.md AR73 (#89): the errors whose arguments are the server's own words (`current`, `prior`, an
// account category) read as whole Estonian sentences. Tested on the shared text layer over the generated catalogue, so
// the annual report page, the generic command form and the assistant's cards all show them.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8'))).messages ?? null;

const shown = (code: string, args: Record<string, string>, locale: 'en' | 'et') => localizeError({ code, message: 'The server message.', args } satisfies TypedError, catalog, locale).message;

describe('annual-report.account-unmapped', () => {
  const args = (column: string) => ({ account: '1700', name: 'Equipment', amount: '100.00', column });

  it.each([
    ['current', 'Kontol 1700 Equipment on aruandeaastal 100,00, kuid see ei lähe ühelegi reale.', 'Account 1700 Equipment has 100.00 in the current year but feeds no line.'],
    ['prior', 'Kontol 1700 Equipment on eelmisel aastal 100,00, kuid see ei lähe ühelegi reale.', 'Account 1700 Equipment has 100.00 in the prior year but feeds no line.'],
  ])('names the %s year in words', (column, et, en) => {
    expect(shown('annual-report.account-unmapped', args(column), 'et')).toBe(et);
    expect(shown('annual-report.account-unmapped', args(column), 'en')).toBe(en);
  });
});

describe('annual-report.mapping-wrong-statement', () => {
  it.each([
    ['asset', 'vara'],
    ['liability', 'kohustis'],
    ['equity', 'omakapital'],
    ['income', 'tulu'],
    ['expense', 'kulu'],
  ])('names the category %s as %s', (category, et) => {
    const args = { account: '1000', category, line: 'REVENUE', statement: 'IS' };

    expect(shown('annual-report.mapping-wrong-statement', args, 'et')).toBe(`Konto 1000 (${et}) ei saa minna aruande IS reale REVENUE.`);
    expect(shown('annual-report.mapping-wrong-statement', args, 'en')).toBe(`Account 1000 (${category}) cannot feed REVENUE on statement IS.`);
  });
});

describe('annual-report.check-failed', () => {
  it.each([
    ['current', 'aruandeaastal'],
    ['prior', 'eelmisel aastal'],
  ])('names the %s year in words', (column, et) => {
    const args = { check: 'balance-sheet-balances', column, left: '900.00', right: '800.00', difference: '100.00' };

    const text = shown('annual-report.check-failed', args, 'et');

    expect(text).toContain(` ei klapi ${et}: 900,00 ja 800,00 erinevad 100,00 võrra.`);
    expect(text).not.toMatch(/current|prior/);
  });
});
