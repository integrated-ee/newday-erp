import { screen, waitFor, within } from '@testing-library/react';
import type { Locale } from '../contracts/types';
import { before, open, part } from '../test/approvalCardPage';
import { ANNE, ApprovalCardServer, effectStep, LABELS, MARI, R1, r1, refusal, stored, type RequestJson } from '../test/approvalCardServer';

/*
 * Spec docs/specs/approval-review-card.md, RV95 and erratum RVA47 (#116), written with the implementation: whoever approves a
 * new company logo sees its picture on the card too, with the texts of #920 (docs/specs/invoice-logo-and-address.md, CL45, CL46).
 */

/** Whether the person may upload logos. */
const may = vi.hoisted(() => ({ upload: true }));

vi.mock('../shell/session', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useSession: () => ({ ...holder.session, operationPermitted: (name: string) => may.upload || name !== 'documents.upload-logo' }) };
});
vi.mock('../auth/AuthProvider', async () => {
  const { holder } = await import('../test/approvalCardHolder');
  return { useAuth: () => ({ user: holder.user, service: { kind: 'dev' }, loading: false, signOut: async () => {}, signInAgain: async () => {} }) };
});

const SET_LOGO = 'documents.set-company-logo';
const CALLED = { en: 'Set company logo', et: 'Määra ettevõtte logo' };
const setLogo = (sha256: string) => stored(SET_LOGO, CALLED, { sha256, length: 7, mediaType: 'image/png', width: 120, height: 40 });
const [HASH, OTHER_HASH] = ['a'.repeat(64), 'b'.repeat(64)];
const WAITS: RequestJson = r1({ labels: CALLED, requestedBy: MARI, onBehalfOf: null, steps: [setLogo(HASH)] });

const picture = () => new Response('picture', { headers: { 'Content-Type': 'image/png' } });
const damaged = () => new Response(JSON.stringify({ errors: refusal(500, 'company-logo.content-damaged').errors }), { status: 500, headers: { 'Content-Type': 'application/json' } });

/** The pictures behind the addresses that the browser made for them. */
const pictures = new Map<string, Blob>();

/** Opens the request's card, where `answer` is what the route of the waiting picture answers; answers what was asked of it. */
function opened(request: RequestJson, answer: () => Response | Promise<Response> = picture, locale: Locale = 'en') {
  const server = new ApprovalCardServer(request);
  server.effect = () => [effectStep({ command: SET_LOGO })];
  const { fetch } = server;
  const asked: string[] = [];
  Object.assign(server, {
    fetch: async (...[input, init]: Parameters<typeof fetch>) => {
      if (!String(input).startsWith('/documents/logo')) return fetch(input, init);
      asked.push(String(input));
      return answer();
    },
  });
  open(server, { locale });
  return asked;
}

beforeEach(() => {
  may.upload = true;
  pictures.clear();
  vi.spyOn(URL, 'createObjectURL').mockImplementation((blob) => {
    const address = `blob:test/${pictures.size + 1}`;
    pictures.set(address, blob as Blob);
    return address;
  });
  vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
});
afterEach(() => vi.restoreAllMocks());

describe('RV95: the picture of a logo that waits', () => {
  it.each([
    ['en', 'What was asked', 'Company logo waiting for approval', 'Set company logo'],
    ['et', 'Mida taotleti', 'Kinnitamist ootav ettevõtte logo', 'Määra ettevõtte logo'],
  ] as const)('stands between the name and the fields of the command that sets it (%s)', async (locale, title, alt, name) => {
    const asked = opened(WAITS, picture, locale);
    const image = await screen.findByRole('img', { name: alt });

    expect(await pictures.get(image.getAttribute('src')!)!.text()).toBe('picture');
    expect(asked).toEqual([`/documents/logo/approvals/${R1}`]);
    const command = within(part(title));
    expect(before(command.getByRole('heading', { name }), image)).toBe(true);
    expect(before(image, command.getByText(HASH))).toBe(true);
  });

  it.each([
    ['en', 'You do not have permission to see this picture.'],
    ['et', 'Sul pole õigust seda pilti näha.'],
  ] as const)('is not asked for by somebody who may not upload logos, and the card says why (T45, %s)', async (locale, told) => {
    may.upload = false;
    const asked = opened(WAITS, picture, locale);

    expect(await screen.findByText(told)).toBeInTheDocument();
    expect(asked).toEqual([]);
    expect(screen.queryByRole('img')).toBeNull();
  });

  it.each([
    ['its bytes are damaged', damaged, 'The stored picture cannot be read.'],
    ['no answer comes', () => Promise.reject(new TypeError('Failed to fetch')), 'The picture could not be loaded.'],
  ])('is a line when %s, and the rest of the card stands', async (_when, answer, told) => {
    opened(WAITS, answer);
    const line = await screen.findByText(told);

    expect(part('What was asked')).toContainElement(line);
    expect(screen.getByText(HASH)).toBeInTheDocument();
    expect(screen.queryByRole('img')).toBeNull();
  });
});

describe('RVA47: which picture, and when', () => {
  it('the card says that it is loading until it is there', async () => {
    let answer = (_: Response) => {};
    const asked = opened(WAITS, () => new Promise((resolve) => (answer = resolve)));
    await screen.findByText(HASH);
    const loading = within(part('What was asked')).getByText('Loading…');
    await waitFor(() => expect(asked).toHaveLength(1));

    answer(picture());

    expect(await screen.findByRole('img')).toBeInTheDocument();
    expect(loading).not.toBeInTheDocument();
  });

  it('a request that sets the logo twice has one, with the command whose logo stays', async () => {
    const customer = stored('customer.create', LABELS.createCustomer, { customerId: '00000000-0000-4000-8000-0000000011c2', name: 'Kohvik OÜ' });
    const asked = opened({ ...WAITS, steps: [setLogo(HASH), customer, setLogo(OTHER_HASH)] });
    const image = await screen.findByRole('img');

    expect(image.closest('li')).toHaveTextContent(OTHER_HASH);
    expect(asked).toHaveLength(1);
  });

  it.each(['approved', 'rejected'] as const)('a request that is %s has none, and nothing is asked for', async (status) => {
    may.upload = false;
    const asked = opened({ ...WAITS, status, decidedBy: ANNE, rejectionReason: status === 'rejected' ? 'incorrect' : null });
    await screen.findByText(HASH);

    expect(screen.queryByText('You do not have permission to see this picture.')).toBeNull();
    expect(asked).toEqual([]);
  });

  it('a request for something else has none', async () => {
    const asked = opened(r1());
    await waitFor(() => expect(screen.getByRole('button', { name: 'Approve' })).toBeEnabled());

    expect(asked).toEqual([]);
    expect(screen.queryByRole('img')).toBeNull();
  });
});
