import { DEV_USERS } from './devUsers';

// docs/specs/reports-and-navigation-ui.md RN68 (#365) and reporting R86: the seeded accountant and admin may read
// reports, so dev sign-in and the mock show Reports in Finance as the real server does.

describe('dev users and reports', () => {
  it.each(['admin@dev', 'accountant@dev'])('%s has reporting.read', (email) => {
    expect(DEV_USERS.find((u) => u.email === email)?.scopes).toContain('reporting.read');
  });

  it('the accountant still has no setup.admin (no Setup section)', () => {
    expect(DEV_USERS.find((u) => u.email === 'accountant@dev')?.scopes).not.toContain('setup.admin');
  });
});
