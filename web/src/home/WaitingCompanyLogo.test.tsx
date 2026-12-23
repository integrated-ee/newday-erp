import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import type { Company, QueueItem } from '../api/client';
import type { CompanyLogoRead, WaitingCompanyLogoClient } from '../api/companyLogo';
import type { Locale, TypedError } from '../contracts/types';
import type { Session } from '../shell/session';
import { HomePage } from '../shell/pages';
import { contractCatalog, deferred, fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';

// Spec docs/specs/invoice-logo-and-address.md CL45, CL46 (#920): the queue on the home page shows the picture of a company
// logo that waits for approval, so that the person who approves it has seen it.

const session: { value: Session | null } = { value: null };

vi.mock('../shell/session', () => ({ useSession: () => session.value }));
vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: null }) }));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const PICTURE = new Blob(['waiting logo'], { type: 'image/png' });
const SECOND = new Blob(['another waiting logo'], { type: 'image/png' });

const item = (id: string, title: string, command: string, status = 'waiting') =>
  ({ id, title, command, actor: { kind: 'person', name: 'Mari' }, createdAt: '2026-12-22T08:12:00Z', status }) as QueueItem;

const LOGO = item('ap-logo', 'Set company logo', 'documents.set-company-logo');
const QUEUE = [item('ap-customer', 'Create customer', 'customer.create'), LOGO, item('no-logo', 'Logo notice', 'documents.set-company-logo', 'notice')];

const urls = new Map<string, Blob>();

const refused = (code: string): CompanyLogoRead => ({ ok: false, error: { code, message: 'The server says no.' } as TypedError });

function given(read: WaitingCompanyLogoClient['getWaitingCompanyLogo'], queue: QueueItem[] = QUEUE, may: readonly string[] = ['documents.upload-logo']) {
  const base = fakeClient();
  base.listQueue.mockImplementation(async () => queue);
  const client = Object.assign(base, { getWaitingCompanyLogo: vi.fn<WaitingCompanyLogoClient['getWaitingCompanyLogo']>(read) });
  session.value = {
    client,
    catalog: contractCatalog,
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    permitted: () => true,
    operationPermitted: (name) => may.includes(name),
  };
  return client;
}

function open(locale: Locale = 'en') {
  return renderIn(
    <MemoryRouter initialEntries={['/']}>
      <Routes>
        <Route path="/" element={<HomePage />} />
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

const row = async (title: string) => (await screen.findByText(title)).closest('tr')!;

const shown = (img: HTMLElement) => urls.get(img.getAttribute('src') ?? '');

beforeEach(() => {
  urls.clear();
  vi.spyOn(URL, 'createObjectURL').mockImplementation((blob) => {
    const url = `blob:test/${urls.size + 1}`;
    urls.set(url, blob as Blob);
    return url;
  });
  vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {});
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('CL45 the picture in the queue', () => {
  it.each([
    ['en', 'Company logo waiting for approval'],
    ['et', 'Kinnitamist ootav ettevõtte logo'],
  ] as const)('is in the row of the waiting logo only, with its alt text (%s)', async (locale, alt) => {
    const client = given(async () => ({ ok: true, logo: PICTURE }));
    open(locale);

    const picture = await within(await row('Set company logo')).findByRole('img', { name: alt });

    expect(shown(picture)).toBe(PICTURE);
    expect(screen.getAllByRole('img')).toEqual([picture]);
    expect(client.getWaitingCompanyLogo.mock.calls).toEqual([['ap-logo', 'demo']]);
  });

  it('each waiting logo shows its own picture, whichever answer comes first', async () => {
    const first = deferred<CompanyLogoRead>();
    given((id) => (id === 'ap-logo' ? first.promise : Promise.resolve({ ok: true, logo: SECOND })), [LOGO, item('ap-2', 'Second logo', 'documents.set-company-logo')]);
    open();

    expect(shown(await within(await row('Second logo')).findByRole('img'))).toBe(SECOND);
    first.resolve({ ok: true, logo: PICTURE });

    expect(shown(await within(await row('Set company logo')).findByRole('img'))).toBe(PICTURE);
  });

  it('is not asked for by a person who may not upload logos', async () => {
    const client = given(async () => ({ ok: true, logo: PICTURE }), QUEUE, []);
    open();

    await row('Set company logo');
    expect(client.getWaitingCompanyLogo).not.toHaveBeenCalled();
    expect(screen.queryAllByRole('img')).toEqual([]);
  });

  it('gives its memory back when the page is left', async () => {
    given(async () => ({ ok: true, logo: PICTURE }));
    const page = open();
    const url = (await screen.findByRole('img')).getAttribute('src');

    page.unmount();

    expect(URL.revokeObjectURL).toHaveBeenCalledWith(url);
  });
});

describe('CL46 no picture to show', () => {
  it.each([
    ['en', 'The stored picture cannot be read.'],
    ['et', 'Salvestatud pilti ei saa lugeda.'],
  ] as const)('says that a damaged picture cannot be read (%s)', async (locale, text) => {
    given(async () => refused('company-logo.content-damaged'));
    open(locale);

    expect(await within(await row('Set company logo')).findByText(text)).toBeInTheDocument();
    expect(screen.queryAllByRole('img')).toEqual([]);
  });

  it.each([
    ['en', 'The picture could not be loaded.'],
    ['et', 'Pilti ei õnnestunud laadida.'],
  ] as const)('says that it could not be loaded, and keeps the queue (%s)', async (locale, text) => {
    given(async () => {
      throw new TypeError('Failed to fetch');
    });
    open(locale);

    expect(await within(await row('Set company logo')).findByText(text)).toBeInTheDocument();
    expect(await row('Create customer')).toBeInTheDocument();
  });

  it.each([
    ['en', 'The picture could not be loaded.'],
    ['et', 'Pilti ei õnnestunud laadida.'],
  ] as const)('CL46a says that it could not be loaded when the browser cannot show the file, and gives its memory back (%s)', async (locale, text) => {
    given(async () => ({ ok: true, logo: PICTURE }));
    open(locale);
    const logo = await row('Set company logo');
    const picture = await within(logo).findByRole('img');
    const url = picture.getAttribute('src');

    fireEvent.error(picture);

    expect(await within(logo).findByText(text)).toBeInTheDocument();
    expect(within(logo).queryByRole('img')).toBeNull();
    expect(URL.revokeObjectURL).toHaveBeenCalledWith(url);
  });

  it('says nothing about an approval that was answered meanwhile', async () => {
    const client = given(async () => ({ ok: true, logo: null }));
    open();

    const logo = await row('Set company logo');
    await waitFor(() => expect(client.getWaitingCompanyLogo).toHaveBeenCalledTimes(1));
    await client.getWaitingCompanyLogo.mock.results[0]!.value;

    expect(within(logo).queryByRole('img')).toBeNull();
    expect(within(logo).queryByText(/picture/i)).toBeNull();
  });
});
