import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { fireEvent, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { Company } from '../api/client';
import type { CompanyLogoClient, CompanyLogoRead, CompanyLogoUpload } from '../api/companyLogo';
import type { AuthUser } from '../auth/auth';
import type { Locale, TypedError } from '../contracts/types';
import type { Session } from '../shell/session';
import { deferred, fakeClient, refused, UUID } from '../test/fixtures';
import { renderIn } from '../test/render';
import { CompanyLogoPage } from './CompanyLogoPage';

// Spec docs/specs/invoice-logo-and-address.md CL35-CL38 (#503): the page /setup/company-logo. The picture chosen and the
// logo in use are `img` elements whose `src` is an object URL; the browser's own decoder is asked through the chosen
// picture's load and error events, which jsdom never fires by itself, so the tests fire them.

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

const DEMO: Company = { id: 'demo', name: 'Demo OÜ', registrationNumber: '12345678', baseCurrency: 'EUR', timeZone: 'Europe/Tallinn' };

const P1 = new Blob(['first logo'], { type: 'image/png' });
const P2 = new Blob(['second logo'], { type: 'image/png' });
const chosen = (name = 'new-logo.png', type = 'image/png') => new File(['second logo'], name, { type });

const error = (code: string, message: string): TypedError => ({ code, message, field: 'file' }) as TypedError;
const DAMAGED: CompanyLogoRead = { ok: false, error: error('company-logo.content-damaged', 'The stored copy of this image cannot be read. Save the picture as a new file and upload that.') };
const has = (logo: Blob | null): CompanyLogoRead => ({ ok: true, logo });
const saved = (changed: boolean, approvalId: string | null = null): CompanyLogoUpload => ({
  ok: true,
  uploaded: { sha256: 'b'.repeat(64), length: 11, mediaType: 'image/png', width: 300, height: 100, changed, approvalId },
});

/** The blob behind each object URL made by the page. */
const urls = new Map<string, Blob>();

/** What the visible pictures show, in order. */
const pictures = () => screen.queryAllByRole('img').map((img) => urls.get(img.getAttribute('src') ?? ''));

/** The picture that shows `file`. */
const pictureOf = (file: Blob) => screen.getAllByRole('img').find((img) => urls.get(img.getAttribute('src') ?? '') === file)!;

/** A client whose reads answer the given logos in turn; the last repeats. */
function given(...reads: CompanyLogoRead[]) {
  const answers = [...reads];
  const logo = {
    getCompanyLogo: vi.fn<CompanyLogoClient['getCompanyLogo']>(async () => (answers.length > 1 ? answers.shift()! : answers[0]!)),
    uploadCompanyLogo: vi.fn<CompanyLogoClient['uploadCompanyLogo']>(async () => saved(true)),
  };
  const client = Object.assign(fakeClient(), logo);
  auth.user = { id: 'p-1', name: 'Dev Admin', email: 'admin@dev', tenant: 'dev', scopes: ['documents.admin'], accessToken: 'dev:admin@dev' };
  session.value = {
    client,
    catalog,
    views: [],
    companies: [DEMO],
    company: DEMO,
    switchCompany: () => {},
    commandLabel: (name) => name,
    userScopes: ['documents.admin'],
    permitted: () => true,
    operationPermitted: () => true,
  };
  return client;
}

function open(locale: Locale = 'en') {
  return renderIn(
    <MemoryRouter initialEntries={['/setup/company-logo']}>
      <Routes>
        <Route path="/setup/company-logo" element={<CompanyLogoPage />} />
      </Routes>
    </MemoryRouter>,
    locale,
  );
}

const button = (name: string) => screen.queryByRole('button', { name });

function fileInput(): HTMLInputElement {
  const input = document.querySelector<HTMLInputElement>('input[type="file"]');
  if (!input) throw new Error('The page has no file input.');
  return input;
}

/** Chooses a file, as after *Upload* or *Replace*; past the input's `accept`, which a person can switch off. */
async function choose(file: File) {
  fireEvent.change(fileInput(), { target: { files: [file] } });
  await waitFor(() => expect(pictures()).toContain(file));
}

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

describe('CL35 the logo now', () => {
  it('shows the logo in use with Replace and Remove', async () => {
    const client = given(has(P1));
    open();

    expect(await screen.findByRole('button', { name: 'Replace' })).toBeInTheDocument();
    expect(button('Remove')).toBeInTheDocument();
    expect(button('Upload')).toBeNull();
    expect(pictures()).toEqual([P1]);
    expect(screen.queryByText('No logo')).toBeNull();
    expect(client.getCompanyLogo.mock.calls[0]![0]).toBe('demo');
  });

  it.each([
    ['en', 'No logo', 'Upload'],
    ['et', 'Logo puudub', 'Laadi üles'],
  ] as const)('says that there is none and offers the upload (%s)', async (locale, none, upload) => {
    given(has(null));
    open(locale);

    expect(await screen.findByText(none)).toBeInTheDocument();
    expect(button(upload)).toBeInTheDocument();
    expect(screen.queryAllByRole('button', { name: /^(Remove|Eemalda)$/ })).toEqual([]);
    expect(pictures()).toEqual([]);
  });

  it.each([
    ['en', 'The stored picture cannot be read.', 'Replace', 'Remove', 'No logo'],
    ['et', 'Salvestatud pilti ei saa lugeda.', 'Asenda', 'Eemalda', 'Logo puudub'],
  ] as const)('CL35a: a stored picture that cannot be read is not "no logo" (%s)', async (locale, text, replace, remove, none) => {
    given(DAMAGED);
    open(locale);

    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(button(replace)).toBeInTheDocument();
    expect(button(remove)).toBeInTheDocument();
    expect(screen.queryByText(none)).toBeNull();
    expect(pictures()).toEqual([]);
  });

  it('a read that fails otherwise never says that there is no logo', async () => {
    const client = given(has(null));
    client.getCompanyLogo.mockRejectedValue(new Error('The network did not answer.'));
    open();

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(screen.queryByText('No logo')).toBeNull();
  });
});

describe('CL35a Remove', () => {
  it.each([
    ['the logo in use', has(P1)],
    ['a logo whose picture cannot be read', DAMAGED],
  ])('removes %s with documents.clear-company-logo and then says No logo', async (_what, before) => {
    const client = given(before, has(null));
    const { user } = open();

    await user.click(await screen.findByRole('button', { name: 'Remove' }));
    // A confirmation, when the page asks for one, has its own Remove in a dialog.
    const dialog = screen.queryByRole('dialog') ?? screen.queryByRole('alertdialog');
    if (dialog) await user.click([...dialog.querySelectorAll('button')].find((b) => b.textContent === 'Remove')!);

    expect(await screen.findByText('No logo')).toBeInTheDocument();
    expect(button('Upload')).toBeInTheDocument();
    expect(client.execute).toHaveBeenCalledTimes(1);
    const [command, payload, company] = client.execute.mock.calls[0]!;
    expect([command, company]).toEqual(['documents.clear-company-logo', 'demo']);
    expect(payload.commandId).toMatch(UUID);
  });

  it('keeps showing the logo and says why when the removal is refused', async () => {
    const client = given(has(P1));
    client.execute.mockResolvedValue(refused(error('company-logo.needs-person', 'Only a person can change the logo.')));
    const { user } = open();

    await user.click(await screen.findByRole('button', { name: 'Remove' }));
    const dialog = screen.queryByRole('dialog') ?? screen.queryByRole('alertdialog');
    if (dialog) await user.click([...dialog.querySelectorAll('button')].find((b) => b.textContent === 'Remove')!);

    expect(await screen.findByText('Only a person can change the logo.')).toBeInTheDocument();
    expect(pictures()).toEqual([P1]);
  });
});

describe('CL36 a new logo', () => {
  it('is shown before it is saved; Save sends it and the page shows what the server has', async () => {
    const client = given(has(P1), has(P2));
    const { user } = open();
    await screen.findByRole('button', { name: 'Replace' });
    const file = chosen();

    await choose(file);
    expect(client.uploadCompanyLogo).not.toHaveBeenCalled();
    fireEvent.load(pictureOf(file));
    await user.click(await screen.findByRole('button', { name: 'Save' }));

    await waitFor(() => expect(pictures()).toEqual([P2]));
    expect(client.uploadCompanyLogo.mock.calls.map((c) => [c[0], c[1]])).toEqual([[file, 'demo']]);
    expect(client.getCompanyLogo).toHaveBeenCalledTimes(2);
    expect(button('Save')).toBeNull();
  });

  it('is sent once, however often Save is pressed', async () => {
    const client = given(has(null), has(P2));
    const answer = deferred<CompanyLogoUpload>();
    client.uploadCompanyLogo.mockReturnValue(answer.promise);
    const { user } = open();
    await screen.findByRole('button', { name: 'Upload' });
    const file = chosen();
    await choose(file);
    fireEvent.load(pictureOf(file));

    await user.dblClick(await screen.findByRole('button', { name: 'Save' }));
    answer.resolve(saved(true));

    await waitFor(() => expect(pictures()).toEqual([P2]));
    expect(client.uploadCompanyLogo).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['en', 'Replace', 'Save', 'This image cannot be shown. Choose another file.'],
    ['et', 'Asenda', 'Salvesta', 'Seda pilti ei saa kuvada. Vali teine fail.'],
  ] as const)('CL36a: a file that the browser cannot draw has no Save and is not sent (%s)', async (locale, replace, save, text) => {
    const client = given(has(P1));
    open(locale);
    await screen.findByRole('button', { name: replace });
    const file = chosen('broken.jpg', 'image/jpeg');

    await choose(file);
    fireEvent.error(pictureOf(file));

    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(button(save)).toBeNull();
    expect(client.uploadCompanyLogo).not.toHaveBeenCalled();
    expect(pictures()).toContain(P1);
  });

  it.each([
    ['en', 'Replace', 'Save', 'Waiting for approval'],
    ['et', 'Asenda', 'Salvesta', 'Ootab kinnitamist'],
  ] as const)('CL36b: a change that waits for approval says so and the logo in use stays (%s)', async (locale, replace, save, text) => {
    const client = given(has(P1));
    client.uploadCompanyLogo.mockResolvedValue(saved(false, 'ap-1'));
    const { user } = open(locale);
    await screen.findByRole('button', { name: replace });
    const file = chosen();
    await choose(file);
    fireEvent.load(pictureOf(file));

    await user.click(await screen.findByRole('button', { name: save }));

    expect(await screen.findByText(text, { exact: false })).toBeInTheDocument();
    expect(pictures()).toEqual([P1]);
  });

  it.each([
    ['company-logo.unreadable', 'The image is damaged, incomplete or has extra data after the picture. Save it as a new file and upload that.'],
    ['company-logo.content-damaged', 'The stored copy of this image cannot be read. Save the picture as a new file and upload that.'],
  ])('CL37: the refusal %s is shown and the current logo stays', async (code, text) => {
    const client = given(has(P1));
    client.uploadCompanyLogo.mockResolvedValue({ ok: false, error: error(code, text) });
    const { user } = open();
    await screen.findByRole('button', { name: 'Replace' });
    const file = chosen();
    await choose(file);
    fireEvent.load(pictureOf(file));

    await user.click(await screen.findByRole('button', { name: 'Save' }));

    expect(await screen.findByText(text)).toBeInTheDocument();
    expect(pictures()).toContain(P1);
  });
});

describe('CL38 what the page says', () => {
  it.each([
    ['en', [/PNG/, /JPEG/, /256 KB/, /2,000 pixels/, /from now on/i, /hidden information/i]],
    ['et', [/PNG/, /JPEG/, /256 KB/, /2000 pikslit/, /edaspidi/i, /peidetud (info|teave)/i]],
  ] as const)('names the types, the limits, the documents it is used on and the hidden information (%s)', async (locale, texts) => {
    given(has(null));
    open(locale);

    await waitFor(() => expect(document.querySelector('input[type="file"]')).not.toBeNull());

    for (const text of texts) expect(document.body.textContent).toMatch(text);
  });
});
