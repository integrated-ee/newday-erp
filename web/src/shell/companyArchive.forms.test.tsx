import { screen, waitFor, within } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { adaptCatalog } from '../api/adapt';
import type { Company } from '../api/client';
import type { AuthUser } from '../auth/auth';
import type { ContractCatalog, Locale } from '../contracts/types';
import { contractCatalog, describedByText, fakeClient, result, UUID } from '../test/fixtures';
import { renderIn } from '../test/render';
import { CommandPage } from './pages';
import type { Session } from './session';

// docs/specs/company-archive.md CA59 (#699): the forms of company.archive and company.unarchive show the command's hint
// (it acts on the company the person is in, whose name is in the top bar) and ask for the reason as other
// [RequiresReason] commands do. Decision 6: the commands have no member; they act on the context's company.
//
// The metadata is given in the server's shape (GET /contracts, as contracts/ui-metadata.json has it) and goes through
// adaptCatalog, so the test also proves that a command-level hint and a command without members reach the form.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('./session', () => ({ useSession: () => session.value }));

const HINT = {
  archive: {
    en: 'Archives the company you are working in; its name is in the top bar. Everything in it can still be looked at; nothing can be changed until it is unarchived.',
    et: 'Arhiveerib ettevõtte, milles sa töötad; selle nimi on ülaribal. Kõike saab edasi vaadata, midagi muuta ei saa enne arhiivist taastamist.',
  },
  unarchive: {
    en: 'Brings the company you are working in back from the archive; its name is in the top bar.',
    et: 'Taastab arhiivist ettevõtte, milles sa töötad; selle nimi on ülaribal.',
  },
  withField: {
    en: 'Sets the note of the record; send expectedVersion to guard against lost updates.',
    et: 'Määrab kirje märkuse; saada expectedVersion, et kaitsta kadunud muudatuste eest.',
  },
  englishOnly: 'Checks that the server answers; nothing is changed.',
} as const;

const commandIdProperty = {
  title: 'Command id',
  description: 'Idempotency key: a new UUID for each intent, reused unchanged when the same command is retried.',
  type: 'string',
  format: 'uuid',
  'x-labels': { en: 'Command id' },
};

/** A kernel command without members, in the generated metadata's shape. */
function rawCommand(name: string, labels: { en: string; et: string }, hints: { en: string; et: string }, keywords: { en: string[]; et: string[] }) {
  return {
    name,
    module: 'kernel',
    tool: name.replace(/[.-]/g, '_'),
    labels,
    hints,
    schema: {
      title: labels.en,
      description: hints.en,
      'x-contract': name,
      'x-module': 'kernel',
      type: 'object',
      properties: { commandId: commandIdProperty },
      required: ['commandId'],
      additionalProperties: false,
      'x-labels': labels,
      'x-hints': hints,
    },
    fields: [],
    scopes: ['setup.admin'],
    keywords,
    requiresReason: true,
  };
}

/**
 * A command with one editable member and a hint written for API callers (as about 15 shipped commands have), in the
 * generated metadata's shape.
 */
function withField() {
  const base = rawCommand('toy.set-note', { en: 'Set note', et: 'Määra märkus' }, HINT.withField, { en: [], et: [] });
  return {
    ...base,
    schema: {
      ...base.schema,
      properties: { note: { title: 'Note', type: 'string', 'x-labels': { en: 'Note', et: 'Märkus' } }, commandId: commandIdProperty },
      required: ['note', 'commandId'],
    },
    fields: [{ path: 'note', kind: 'text', required: true, nullable: false, labels: { en: 'Note', et: 'Märkus' }, hints: {}, scale: null, options: null }],
    module: 'toy',
    requiresReason: false,
  };
}

const adapted = adaptCatalog({
  version: '1',
  languages: ['en', 'et'],
  commands: [
    rawCommand('company.archive', { en: 'Archive company', et: 'Arhiveeri ettevõte' }, HINT.archive, { en: ['archive', 'hide'], et: ['arhiveeri', 'peida'] }),
    rawCommand('company.unarchive', { en: 'Unarchive company', et: 'Taasta ettevõte arhiivist' }, HINT.unarchive, { en: ['unarchive'], et: ['taasta'] }),
    withField(),
    { ...rawCommand('toy.ping', { en: 'Ping', et: 'Pingi' }, { en: HINT.englishOnly, et: '' }, { en: [], et: [] }), hints: { en: HINT.englishOnly } },
  ],
  queries: [],
});
const catalog: ContractCatalog = { ...contractCatalog, commands: [...contractCatalog.commands, ...adapted.commands] };

const demo: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn', archived: false };

function given(command: string, locale: Locale = 'en') {
  const client = fakeClient();
  client.execute.mockResolvedValue(result({ status: 'committed' }));
  auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes: ['setup.admin'], accessToken: 'dev:admin@dev' };
  session.value = {
    client,
    catalog,
    views: [],
    companies: [demo],
    company: demo,
    switchCompany: () => {},
    commandLabel: (name) => catalog.commands.find((c) => c.name === name)?.label[locale] ?? name,
  };
  const router = createMemoryRouter([{ path: '/commands/:name', element: <CommandPage /> }], { initialEntries: [`/commands/${command}`] });
  const utils = renderIn(<RouterProvider router={router} />, locale);
  return { client, ...utils };
}

describe('CA59: the forms of company.archive and company.unarchive', () => {
  it.each([
    ['company.archive', 'Archive company', HINT.archive.en],
    ['company.unarchive', 'Unarchive company', HINT.unarchive.en],
  ])('CA59 %s shows its hint that it acts on the company the person is in', async (command, label, hint) => {
    given(command);

    const form = await screen.findByRole('form', { name: label });
    expect(document.body).toHaveTextContent(hint);
    // The hint is the command's, not the Reason field's own help.
    expect(describedByText(within(form).getByRole('textbox', { name: /^Reason/ }))).not.toContain(hint);
  });

  it.each([
    ['company.archive', 'Arhiveeri ettevõte', HINT.archive],
    ['company.unarchive', 'Taasta ettevõte arhiivist', HINT.unarchive],
  ])('CA59 %s in Estonian shows the Estonian hint and no English one', async (command, label, hint) => {
    given(command, 'et');

    await screen.findByRole('form', { name: label });
    expect(document.body).toHaveTextContent(hint.et);
    expect(document.body).not.toHaveTextContent(hint.en);
  });

  it.each([
    ['company.archive', 'Archive company'],
    ['company.unarchive', 'Unarchive company'],
  ])('CA59 %s asks for a required multi-line Reason and posts nothing without one', async (_command, label) => {
    const { user, client } = given(_command);
    const form = await screen.findByRole('form', { name: label });

    const reason = within(form).getByRole('textbox', { name: /^Reason/ });
    expect(reason.tagName).toBe('TEXTAREA');
    expect(reason).toHaveAttribute('aria-required', 'true');

    await user.click(within(form).getByRole('button', { name: label }));

    await waitFor(() => expect(describedByText(reason)).toContain('Required.'));
    expect(client.execute).not.toHaveBeenCalled();
  });

  it.each([
    ['company.archive', 'Archive company', 'Trial copy'],
    ['company.unarchive', 'Unarchive company', 'Back in use'],
  ])('CA59 %s posts only a command id and the reason, in the company the person is in', async (command, label, why) => {
    const { user, client } = given(command);
    const form = await screen.findByRole('form', { name: label });

    await user.type(within(form).getByRole('textbox', { name: /^Reason/ }), why);
    await user.click(within(form).getByRole('button', { name: label }));

    await waitFor(() => expect(client.execute).toHaveBeenCalledTimes(1));
    const [name, payload, companyId] = client.execute.mock.calls[0]!;
    expect(name).toBe(command);
    expect(companyId).toBe('demo');
    expect(payload['commandId'], 'a command without members still carries its idempotency key').toMatch(UUID);
    expect(payload['provenance']).toEqual({ reason: why });
    expect(Object.keys(payload).sort(), 'no company id or other member: the command acts on the context\'s company (decision 6)').toEqual(['commandId', 'provenance']);
  });

  it('CA59 in Estonian the reason is Põhjus, required', async () => {
    const { user, client } = given('company.archive', 'et');
    const form = await screen.findByRole('form', { name: 'Arhiveeri ettevõte' });

    const reason = within(form).getByRole('textbox', { name: /^Põhjus/ });
    expect(reason).toHaveAttribute('aria-required', 'true');
    await user.click(within(form).getByRole('button', { name: 'Arhiveeri ettevõte' }));

    await waitFor(() => expect(describedByText(reason)).toContain('Kohustuslik väli.'));
    expect(client.execute).not.toHaveBeenCalled();
  });
});

// Review finding on CA59 (decision, commit 3c36f484): only a form with nothing to fill in shows its command's hint, in
// the person's language. Forms with fields show no command hint: about 15 shipped commands have hints written for API
// callers, mostly in English only. The Reason box does not count as something to fill in (company.archive has one and
// shows its hint).
describe('CA59: which forms show their command\'s hint', () => {
  it.each([
    ['en', 'Set note'],
    ['et', 'Määra märkus'],
  ] as const)('CA59 (%s) a command with an editable field does not show its hint', async (locale, label) => {
    given('toy.set-note', locale);

    const form = await screen.findByRole('form', { name: label });
    // Precondition: the form really has a field to fill in.
    expect(within(form).getByRole('textbox', { name: locale === 'en' ? /^Note/ : /^Märkus/ })).toBeVisible();
    expect(document.body).not.toHaveTextContent(HINT.withField.en);
    expect(document.body).not.toHaveTextContent(HINT.withField.et);
  });

  it('CA59 (en) a command without members shows its English-only hint in the English app', async () => {
    given('toy.ping');

    await screen.findByRole('form', { name: 'Ping' });
    expect(document.body).toHaveTextContent(HINT.englishOnly);
  });

  it('CA59 (et) a command without members whose hint is English only shows no hint in the Estonian app, not the English text', async () => {
    // "In the person's language": no English developer text in the Estonian app. Note that the app's general rule for
    // metadata text (i18n `text()` / `localize`, and serverText for errors) falls back to the other language; the hint
    // must not use that fallback.
    given('toy.ping', 'et');

    await screen.findByRole('form', { name: 'Pingi' });
    expect(document.body).not.toHaveTextContent(HINT.englishOnly);
  });
});
