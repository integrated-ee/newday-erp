import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { TypedError } from '../contracts/types';
import { localizeError } from './serverText';

// docs/specs/ui-permissions.md U72 (#244): a missing permission is not something the person can fix by running a
// command, so the refusal shows no "Next step": the server suggests none and the generated catalogue has no next step
// for auth.missing-scope. (The issue's refusal said "Sign in again and request 'setup.admin'".)

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

describe('auth.missing-scope has no next step (U72)', () => {
  it('the generated catalogue has no next step for it', () => {
    const entry = catalog.messages?.errors['auth.missing-scope'];
    expect(entry, 'precondition: the catalogue has the refusal').toBeDefined();
    expect(entry?.nextStep).toBeUndefined();
  });

  it.each(['en', 'et'] as const)('shown in %s: a message in plain words and no next step', (locale) => {
    const error: TypedError = {
      code: 'auth.missing-scope',
      message: "The command 'account.create' needs the scope 'setup.admin', which the token does not carry. Sign in again and request 'setup.admin'.",
      rule: 'setup.admin',
      args: { command: 'account.create', scope: 'setup.admin' },
      suggestion: null,
    };
    const shown = localizeError(error, catalog.messages ?? null, locale, { commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label[locale] ?? name });
    expect(shown.nextStep).toBeNull();
    expect(shown.message).not.toMatch(/token|scope|sign in again|setup\.admin|account\.create/i);
  });
});
