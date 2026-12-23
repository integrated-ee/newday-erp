import { screen } from '@testing-library/react';
import type { ApiClient } from '../api/client';
import type { Locale, TypedError } from '../contracts/types';
import { localizeError } from '../i18n/serverText';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { realCatalog } from '../test/warningFixtures';
import { SessionProvider, useSession } from './session';

/*
 * Spec docs/specs/approval-review-card.md, RVA37 (#116), written with the implementation: a refusal names in the reader's words a
 * command that nobody can send but somebody can approve, and the operation that is the right to it. Over the contracts as generated.
 */

const state: { client: ApiClient } = { client: undefined as never };
vi.mock('../api/http', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../api/http')>()),
  HttpApiClient: vi.fn(function HttpApiClient() {
    return state.client;
  }),
}));
vi.mock('../auth/AuthProvider', () => ({
  useAuth: () => ({
    service: { getUser: async () => null },
    signInAgain: async () => {},
    user: { id: 'p-1', name: 'Dev Accountant', email: 'accountant@dev', tenant: 'dev', scopes: [], accessToken: 'dev:accountant@dev' },
  }),
}));

const refusals: TypedError[] = [
  { code: 'auth.missing-scope', message: '', args: { command: 'documents.upload-logo', scope: 'documents.admin' } },
  { code: 'approval.asker-not-permitted', message: '', args: { command: 'documents.set-company-logo' } },
];

function Probe({ locale }: { locale: Locale }) {
  const { catalog, commandLabel } = useSession();
  return (
    <>
      <p data-testid="sent">{commandLabel('documents.clear-company-logo')}</p>
      <p data-testid="unknown">{commandLabel('gone.pack')}</p>
      {refusals.map((refusal) => (
        <p key={refusal.code} data-testid={refusal.code}>
          {localizeError(refusal, catalog.messages, locale, { commandLabel }).message}
        </p>
      ))}
    </>
  );
}

it.each([
  ['en', 'Remove company logo', 'Upload company logo', 'Set company logo'],
  ['et', 'Eemalda ettevõtte logo', 'Laadi üles ettevõtte logo', 'Määra ettevõtte logo'],
] as const)('RVA37 (%s): the refusals name the logo and its upload', async (locale, clear, upload, set) => {
  const client = fakeClient();
  client.getContracts.mockResolvedValue(realCatalog);
  client.listCompanies.mockResolvedValue([{ id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR' }]);
  state.client = client;

  renderIn(
    <SessionProvider apiBaseUrl="/api">
      <Probe locale={locale} />
    </SessionProvider>,
    locale,
  );

  expect(await screen.findByTestId('sent')).toHaveTextContent(clear);
  expect(screen.getByTestId('auth.missing-scope')).toHaveTextContent(upload);
  expect(screen.getByTestId('approval.asker-not-permitted')).toHaveTextContent(set);
  for (const { code } of refusals) expect(screen.getByTestId(code)).not.toHaveTextContent('documents.');
  // What nobody names keeps its contract name.
  expect(screen.getByTestId('unknown')).toHaveTextContent('gone.pack');
});
