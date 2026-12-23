import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { parseJsonExact } from '../api/adapt';
import { adaptCellExplanation, adaptGlDetailPage, ReportRequestError, type CellExplanation, type GlDetailPage } from '../api/reports';
import type { AuthUser } from '../auth/auth';
import type { Session } from '../shell/session';
import { deferred } from '../test/fixtures';
import { EXPLAIN_1200_CLOSING_JSON, GL_MARCH_JSON, GL_PAGE_1_JSON, GL_PAGE_2_JSON } from '../test/reportFixtures';
import { DEMO, READER_SCOPES, renderReports, reportsClient, rowOf, sessionWith, userWith } from '../test/reportPages';

// Review of #365 (code-reviewer): the G/L detail's CSV and printout cover the whole period (M2), a late Show more
// never overwrites a newer run (M3), the explain dialog never shows another cell's answer and localises refusals
// (minor 2), an empty date asks nothing (minor 3), Show documents names what it controls (minor 4), and a company
// zone the browser does not know does not break the page (minor 1).

const auth: { user: AuthUser | null } = { user: null };
const session: { value: Session | null } = { value: null };

vi.mock('../auth/AuthProvider', () => ({ useAuth: () => ({ user: auth.user }) }));
vi.mock('../shell/session', () => ({ useSession: () => session.value }));

function given(company = DEMO) {
  const client = reportsClient();
  auth.user = userWith(READER_SCOPES);
  session.value = sessionWith(client, READER_SCOPES, company);
  return client;
}

const GL_URL = '/reports/gl-detail?from=2026-03-01&to=2026-04-30&accounts=1000..1999';
const TB_URL = '/reports/run/TB?from=2026-03-01&to=2026-03-31';
const page = (json: string) => adaptGlDetailPage(parseJsonExact(json));

/** Captures the CSV a download saves. */
function captureDownloads() {
  const blobs: Blob[] = [];
  const names: string[] = [];
  const urlApi = URL as unknown as { createObjectURL?: (b: Blob) => string; revokeObjectURL?: (u: string) => void };
  const create = urlApi.createObjectURL;
  const revoke = urlApi.revokeObjectURL;
  urlApi.createObjectURL = (blob: Blob) => {
    blobs.push(blob);
    return 'blob:csv';
  };
  urlApi.revokeObjectURL = () => {};
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
    names.push(this.download);
  });
  return {
    blobs,
    names,
    restore: () => {
      click.mockRestore();
      urlApi.createObjectURL = create;
      urlApi.revokeObjectURL = revoke;
    },
  };
}

describe('M2 the G/L detail CSV and printout are never silently partial', () => {
  it('while more lines exist a notice says only the first lines are shown', async () => {
    const client = given();
    client.glDetail.mockResolvedValueOnce(page(GL_PAGE_1_JSON));
    renderReports([GL_URL]);
    await screen.findByRole('heading', { name: '1000 Bank' });

    expect(screen.getByText('Not every line is shown yet (1 so far). Show more adds the rest; Download CSV reads them first.')).toBeInTheDocument();
    // The printout says it without the screen's buttons.
    expect(screen.getByText('Not every line of the period is printed here (1 shown).')).toHaveClass('print-only');
  });

  it('Download CSV reads the remaining pages first, with the same parameters, and the file holds every line', async () => {
    const client = given();
    client.glDetail.mockResolvedValueOnce(page(GL_PAGE_1_JSON)).mockResolvedValueOnce(page(GL_PAGE_2_JSON));
    const downloads = captureDownloads();
    try {
      const { user } = renderReports([GL_URL]);
      await screen.findByRole('heading', { name: '1000 Bank' });

      await user.click(screen.getByRole('button', { name: 'Download CSV' }));

      await waitFor(() => expect(downloads.names).toEqual(['gl-detail-2026-03-01-2026-04-30.csv']));
      expect(client.glDetail.mock.calls[1]![0]).toMatchObject({ from: '2026-03-01', to: '2026-04-30', accounts: '1000..1999', after: 'cursor-1' });
      expect(client.glDetail.mock.calls[1]![0].limit).toBe(5000);
      const csv = await downloads.blobs[0]!.text();
      // Page 1's line, then page 2's, each exactly once, under one opening and one closing per account.
      // Blob.text() decodes UTF-8 and drops the byte order mark.
      expect(csv.replace(new RegExp(`^${String.fromCharCode(0xfeff)}`), '').slice(0, -2).split('\r\n')).toEqual([
        'Account,Date,Document,Description,Debit,Credit,Balance',
        '1000 Bank,,,Opening balance,,,2500.00',
        '1000 Bank,2026-04-02,PAY-1,PAY-1,1240.00,,3740.00',
        '1000 Bank,2026-04-15,SAL-1,SAL-1,,800.00,2940.00',
        '1000 Bank,,,Closing balance,1240.00,800.00,2940.00',
        '1200 Receivables,,,Opening balance,,,0.00',
        '1200 Receivables,2026-03-10,INV-1,INV-1,1240.00,,1240.00',
        '1200 Receivables,2026-04-02,PAY-1,PAY-1,,1240.00,0.00',
        '1200 Receivables,,,Closing balance,1240.00,1240.00,0.00',
      ]);
      // The page itself stays as it was: Show more is still the way to see the rest on screen.
      expect(screen.getByRole('button', { name: 'Show more' })).toBeInTheDocument();
    } finally {
      downloads.restore();
    }
  });

  it('when the remaining lines cannot be read nothing is saved and the page says so', async () => {
    const client = given();
    client.glDetail.mockResolvedValueOnce(page(GL_PAGE_1_JSON)).mockRejectedValueOnce(new Error('offline'));
    const downloads = captureDownloads();
    try {
      const { user } = renderReports([GL_URL]);
      await screen.findByRole('heading', { name: '1000 Bank' });

      await user.click(screen.getByRole('button', { name: 'Download CSV' }));

      expect(await screen.findByText('Could not read every line for the CSV. Try again.')).toBeInTheDocument();
      expect(downloads.names).toEqual([]);
    } finally {
      downloads.restore();
    }
  });
});

describe('M2 the CSV cap and a new run', () => {
  it('a period that never ends at the cap: 20 more pages at most, then the message and no file', async () => {
    const client = given();
    client.glDetail.mockResolvedValue(page(GL_PAGE_1_JSON));
    const downloads = captureDownloads();
    try {
      const { user } = renderReports([GL_URL]);
      await screen.findByRole('heading', { name: '1000 Bank' });

      await user.click(screen.getByRole('button', { name: 'Download CSV' }));

      expect(await screen.findByText(/^The CSV would hold more than \d+ lines\. Narrow the period or the accounts\.$/)).toBeInTheDocument();
      expect(client.glDetail).toHaveBeenCalledTimes(21);
      expect(downloads.names).toEqual([]);
    } finally {
      downloads.restore();
    }
  });

  it('a CSV still reading when a new Run starts saves nothing and reports no failure', async () => {
    const client = given();
    const reading = deferred<GlDetailPage>();
    client.glDetail.mockResolvedValueOnce(page(GL_PAGE_1_JSON)).mockReturnValueOnce(reading.promise).mockResolvedValueOnce(page(GL_MARCH_JSON));
    const downloads = captureDownloads();
    try {
      const { user } = renderReports([GL_URL]);
      await screen.findByRole('heading', { name: '1000 Bank' });

      await user.click(screen.getByRole('button', { name: 'Download CSV' }));
      await waitFor(() => expect(client.glDetail).toHaveBeenCalledTimes(2));
      fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-03-31' } });
      await user.click(screen.getByRole('button', { name: 'Run' }));
      await screen.findByText('No entries in the period.');

      reading.resolve(page(GL_PAGE_2_JSON));
      await reading.promise;
      await new Promise((r) => setTimeout(r, 0));

      expect(downloads.names).toEqual([]);
      expect(screen.queryByText('Could not read every line for the CSV. Try again.')).not.toBeInTheDocument();
      expect((client.glDetail.mock.calls[1]![2] as AbortSignal).aborted).toBe(true);
    } finally {
      downloads.restore();
    }
  });

  it('while the CSV is being read its button is aria-disabled, ignores clicks and keeps the focus', async () => {
    const client = given();
    const reading = deferred<GlDetailPage>();
    client.glDetail.mockResolvedValueOnce(page(GL_PAGE_1_JSON)).mockReturnValueOnce(reading.promise);
    const downloads = captureDownloads();
    try {
      const { user } = renderReports([GL_URL]);
      await screen.findByRole('heading', { name: '1000 Bank' });
      const button = screen.getByRole('button', { name: 'Download CSV' });

      await user.click(button);
      await waitFor(() => expect(button).toHaveAttribute('aria-disabled', 'true'));
      await user.click(button);

      expect(client.glDetail).toHaveBeenCalledTimes(2);
      expect(button).toHaveFocus();
      reading.resolve(page(GL_PAGE_2_JSON));
      await waitFor(() => expect(downloads.names).toHaveLength(1));
      expect(button).not.toHaveAttribute('aria-disabled');
    } finally {
      downloads.restore();
    }
  });
});

describe('M3 a late Show more answer never overwrites a newer run', () => {
  it('Show more answers after a new Run: the new run stays', async () => {
    const client = given();
    const late = deferred<GlDetailPage>();
    client.glDetail
      .mockResolvedValueOnce(page(GL_PAGE_1_JSON))
      .mockReturnValueOnce(late.promise)
      .mockResolvedValueOnce(page(GL_MARCH_JSON));
    const { user } = renderReports([GL_URL]);
    await screen.findByRole('heading', { name: '1000 Bank' });

    await user.click(screen.getByRole('button', { name: 'Show more' }));
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '2026-03-31' } });
    await user.click(screen.getByRole('button', { name: 'Run' }));
    await waitFor(() => expect(client.glDetail).toHaveBeenCalledTimes(3));
    await screen.findByText('No entries in the period.');

    late.resolve(page(GL_PAGE_2_JSON));
    await late.promise;
    await new Promise((r) => setTimeout(r, 0));

    const bank = screen.getByRole('heading', { name: '1000 Bank' }).closest('section')!;
    expect(within(bank).getByText('No entries in the period.')).toBeInTheDocument();
    expect(() => rowOf(bank, '2026-04-15')).toThrow();
    expect(client.glDetail.mock.calls[1]![2]).toBeInstanceOf(AbortSignal);
    expect((client.glDetail.mock.calls[1]![2] as AbortSignal).aborted).toBe(true);
  });
});

describe('minor 2 the explain dialog', () => {
  it('another cell never shows the previous cell answer while its own is coming', async () => {
    const client = given();
    const second = deferred<CellExplanation>();
    client.explainReportCell.mockResolvedValueOnce(adaptCellExplanation(parseJsonExact(EXPLAIN_1200_CLOSING_JSON))).mockReturnValueOnce(second.promise);
    const { user } = renderReports([TB_URL]);
    const table = await screen.findByRole('table', { name: 'Trial balance' });

    await user.click(within(rowOf(table, '1200 Receivables').querySelectorAll('td')[4] as HTMLElement).getByRole('button'));
    const dialog = await screen.findByRole('dialog', { name: '1200 Receivables · Closing balance' });
    await within(dialog).findByText(/1,240\.00 EUR/);
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    // Every text the page adds or removes from here on: a stale answer shown even for one commit would be recorded.
    const seen: string[] = [];
    const observer = new MutationObserver((records) => {
      for (const record of records) {
        for (const node of [...record.addedNodes, ...record.removedNodes]) seen.push(node.textContent ?? '');
        if (record.type === 'characterData') seen.push(record.target.textContent ?? '');
      }
    });
    observer.observe(document.body, { childList: true, subtree: true, characterData: true });
    try {
      await user.click(within(rowOf(table, '4000 Purchases').querySelectorAll('td')[1] as HTMLElement).getByRole('button'));
      const next = await screen.findByRole('dialog', { name: '4000 Purchases · Debit' });
      expect(within(next).getByText('Loading…')).toBeInTheDocument();
      await new Promise((r) => setTimeout(r, 0));
    } finally {
      observer.disconnect();
    }

    expect(seen.some((text) => text.includes('Purchases'))).toBe(true);
    expect(seen.filter((text) => text.includes('1,240.00 EUR'))).toEqual([]);
  });

  it('a 403 says the person may not read reports; a typed refusal is shown in the UI language', async () => {
    const client = given();
    client.explainReportCell
      .mockRejectedValueOnce(new ReportRequestError('Forbidden', 403, [{ code: 'auth.missing-scope', message: 'Reading reports needs the scope reporting.read.', rule: 'reporting.read' }]))
      .mockRejectedValueOnce(new ReportRequestError('Refused', 400, [{ code: 'report.period-invalid', message: "The period's start must not be after its end.", field: 'from' }]));
    const { user } = renderReports([TB_URL]);
    const table = await screen.findByRole('table', { name: 'Trial balance' });
    const amount = within(rowOf(table, '1200 Receivables').querySelectorAll('td')[4] as HTMLElement).getByRole('button');

    await user.click(amount);
    expect(await within(await screen.findByRole('dialog')).findByText('You do not have permission to read reports.')).toBeInTheDocument();
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    await user.click(within(rowOf(table, '1000 Bank').querySelectorAll('td')[4] as HTMLElement).getByRole('button'));
    expect(await within(await screen.findByRole('dialog')).findByText("The period's start must not be after its end.")).toBeInTheDocument();
  });
});

describe('minor 3 an empty date asks nothing', () => {
  it('a statement: Run with an empty From says so and sends no request', async () => {
    const client = given();
    const { user } = renderReports([TB_URL]);
    await screen.findByRole('table', { name: 'Trial balance' });

    fireEvent.change(screen.getByLabelText('From'), { target: { value: '' } });
    await user.click(screen.getByRole('button', { name: 'Run' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Enter a valid date.');
    expect(screen.getByLabelText('From')).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByLabelText('From')).toHaveFocus();
    expect(client.runReport).toHaveBeenCalledTimes(1);
  });

  it('the G/L detail and an aged report too', async () => {
    const client = given();
    const gl = renderReports([GL_URL]);
    await screen.findByRole('heading', { name: '1000 Bank' });
    fireEvent.change(screen.getByLabelText('To'), { target: { value: '' } });
    await gl.user.click(screen.getByRole('button', { name: 'Run' }));
    expect(await screen.findByText('Enter a valid date.')).toBeInTheDocument();
    expect(client.glDetail).toHaveBeenCalledTimes(1);
    expect(screen.getByLabelText('To')).toHaveFocus();
    gl.unmount();

    const aged = renderReports(['/reports/aged/receivables?asOf=2026-11-30']);
    await screen.findByRole('table', { name: 'Aged receivables' });
    fireEvent.change(screen.getByLabelText('As of'), { target: { value: '' } });
    await aged.user.click(screen.getByRole('button', { name: 'Run' }));
    expect(await screen.findByText('Enter a valid date.')).toBeInTheDocument();
    expect(client.agedReport).toHaveBeenCalledTimes(1);
    expect(screen.getByLabelText('As of')).toHaveFocus();
  });
});

describe('minor 4 Show documents', () => {
  it('is described by its party and controls the party rows', async () => {
    given();
    const { user } = renderReports(['/reports/aged/receivables?asOf=2026-11-30']);
    const table = await screen.findByRole('table', { name: 'Aged receivables' });
    const toggle = within(rowOf(table, 'Acme OÜ')).getByRole('button', { name: 'Show documents' });

    expect(toggle).toHaveAccessibleDescription('Acme OÜ');
    const controlled = (toggle.getAttribute('aria-controls') ?? '').split(' ').map((id) => document.getElementById(id));
    expect(controlled).toHaveLength(2);
    expect(controlled.every((row) => row !== null && row.hidden)).toBe(true);

    await user.click(toggle);

    expect(controlled.every((row) => row !== null && !row.hidden)).toBe(true);
    expect(within(controlled[0]!).getByRole('link', { name: 'SI-1' })).toBeInTheDocument();
  });
});

describe('minor 1 a company zone the browser does not know', () => {
  it('the As known at line still shows', async () => {
    given({ ...DEMO, timeZone: 'Mars/Olympus_Mons' });
    renderReports([`${TB_URL}&knownAt=2026-05-01T10:00:00Z`]);
    await screen.findByRole('table', { name: 'Trial balance' });

    expect(screen.getByText(/^As known at 2026-05-01 /)).toBeInTheDocument();
  });
});
