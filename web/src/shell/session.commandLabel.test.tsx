import { screen } from '@testing-library/react';
import { contractCatalog, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { SessionProvider, useSession } from './session';

// docs/specs/explain-palette-et.md E35 (#1022): the pages name a command with the session's `commandLabel`, so a command that no
// form offers (the kernel's own, an internal one) is named there too.

const state: { client: unknown } = { client: undefined };
vi.mock('../api/http', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../api/http')>()),
  HttpApiClient: vi.fn(function HttpApiClient() {
    return state.client;
  }),
}));
const auth = { service: { getUser: async () => null }, signInAgain: async () => {}, user: { id: 'p-1', name: 'Dev', email: 'admin@dev', tenant: 'dev', scopes: [], accessToken: 'dev:x' } };
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => auth }));

function Names() {
  const { commandLabel } = useSession();
  return <p>{['period.open', 'sales.post-invoice', 'partner.unknown'].map(commandLabel).join(' / ')}</p>;
}

it.each([
  ['en', 'Open period / Post sales invoice / partner.unknown'],
  ['et', 'Ava periood / Väljasta müügiarve / partner.unknown'],
] as const)('the session names a command that is only named, one that is offered and an unknown one (%s)', async (locale, shown) => {
  const client = fakeClient();
  client.getContracts.mockResolvedValue({
    ...contractCatalog,
    commands: [{ name: 'sales.post-invoice', module: 'sales', label: { en: 'Post sales invoice', et: 'Väljasta müügiarve' }, fields: [], simulate: true, scopes: [] }],
    messages: { errors: {}, facts: {}, values: {}, scopes: {}, commands: { 'period.open': { en: 'Open period', et: 'Ava periood' } } },
  });
  client.listCompanies.mockResolvedValue([{ id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' }]);
  state.client = client;
  renderIn(
    <SessionProvider apiBaseUrl="/api">
      <Names />
    </SessionProvider>,
    locale,
  );
  expect(await screen.findByText(shown)).toBeInTheDocument();
});
