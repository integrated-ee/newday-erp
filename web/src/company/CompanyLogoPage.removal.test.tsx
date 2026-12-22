import { screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import type { CompanyLogoClient, CompanyLogoRead } from '../api/companyLogo';
import type { CommandResult } from '../contracts/types';
import type { Session } from '../shell/session';
import { fakeClient } from '../test/fixtures';
import { renderIn } from '../test/render';
import { QUEUE_HREF } from '../widgets/ApprovalNotice';
import { CompanyLogoPage } from './CompanyLogoPage';

// Spec docs/specs/invoice-logo-and-address.md CL35a, CL36b (#503): what the page says after Remove comes from the command's
// answer (#812), never from what the page reads afterwards.

const session: { value: Partial<Session> | null } = { value: null };
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

const MINE = new Blob(['mine'], { type: 'image/png' });
const THEIRS = new Blob(['theirs'], { type: 'image/png' });
const urls = new Map<string, Blob>();
const pictures = () => screen.queryAllByRole('img').map((img) => urls.get(img.getAttribute('src') ?? ''));
const answer = (more: Partial<CommandResult>): CommandResult => ({ status: 'committed', commandId: 'c-1', events: [], journalLines: [], numbers: [], errors: [], warnings: [], ...more });

function open(result: CommandResult, ...reads: (CompanyLogoRead | Error)[]) {
  const getCompanyLogo = vi.fn<CompanyLogoClient['getCompanyLogo']>(async () => {
    const next = reads.length > 1 ? reads.shift()! : reads[0]!;
    if (next instanceof Error) throw next;
    return next;
  });
  const client = Object.assign(fakeClient(), { getCompanyLogo, uploadCompanyLogo: vi.fn<CompanyLogoClient['uploadCompanyLogo']>() });
  client.execute.mockResolvedValue(result);
  session.value = { client, company: { id: 'demo', name: 'Demo OÜ' } as Session['company'], permitted: () => true, operationPermitted: () => true };
  return { getCompanyLogo, ...renderIn(<MemoryRouter><CompanyLogoPage /></MemoryRouter>, 'en') };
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

describe('Remove', () => {
  it('a held removal waits for approval, links to the queue and keeps the logo in use', async () => {
    const { user, getCompanyLogo } = open(answer({ status: 'pending-approval', approvalId: 'ap-1' }), { ok: true, logo: MINE });

    await user.click(await screen.findByRole('button', { name: 'Remove' }));

    const notice = await screen.findByText(/Waiting for approval/);
    expect(notice).toHaveAttribute('data-approval-id', 'ap-1');
    expect(notice.querySelector('a')).toHaveAttribute('href', QUEUE_HREF);
    expect(screen.queryByText(/The logo is removed/)).toBeNull();
    expect(pictures()).toEqual([MINE]);
    expect(getCompanyLogo).toHaveBeenCalledTimes(1);
  });

  it('a removal whose re-read fails is still removed, and the failed read is said too', async () => {
    const { user } = open(answer({}), { ok: true, logo: MINE }, new Error('The network did not answer.'));

    await user.click(await screen.findByRole('button', { name: 'Remove' }));

    expect(await screen.findByText('The logo is removed.')).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('The logo could not be read.');
    expect(screen.queryByText(/Waiting for approval/)).toBeNull();
    expect(pictures()).toEqual([]);
  });

  it('a logo that a colleague uploaded in between is shown as theirs, not as a removal that waits', async () => {
    const { user } = open(answer({}), { ok: true, logo: MINE }, { ok: true, logo: THEIRS });

    await user.click(await screen.findByRole('button', { name: 'Remove' }));

    expect(await screen.findByText('The logo is removed. Somebody has uploaded another one since.')).toBeInTheDocument();
    expect(screen.queryByText(/Waiting for approval/)).toBeNull();
    expect(pictures()).toEqual([THEIRS]);
  });
});
