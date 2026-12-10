import { StatementUploadError } from './bank';
import { fileNameFromDisposition } from './downloads';
import { ApiError, HttpApiClient } from './http';

// docs/specs/bank-web.md BW60-BW63, BW69 and BW51 (#370) on the HTTP client: the statement upload sends the file as
// multipart field `file` to POST /bank/statements (with `?simulate=true` for the preview), with the token and the
// company, and keeps the amounts exact; a refusal rejects with the server's typed errors. A record's download GETs its
// route and takes the file name from Content-Disposition.

const preview = `{
  "contentHash": "sha256:${'a'.repeat(64)}",
  "format": "camt.053",
  "simulated": true,
  "statements": [
    {
      "statementId": "LHV-UP-1", "iban": "EE367700771000000001", "bankAccount": "LHV", "commandId": null, "committed": false,
      "errors": [], "contentHash": "sha256:${'b'.repeat(64)}",
      "preview": {
        "fromDate": "2026-11-05", "toDate": "2026-11-05", "currency": "EUR", "openingBalance": 100.00, "closingBalance": 97.50,
        "lines": [
          { "line": 1, "bookingDate": "2026-11-05", "amount": -2.50, "bankReference": "F1", "counterpartyName": null, "reference": null,
            "remittanceText": "Teenustasu", "duplicateOf": null, "proposal": null, "proposalPartyName": null }
        ]
      }
    },
    {
      "statementId": "UNKNOWN-1", "iban": "EE231010220000000001", "bankAccount": null, "commandId": null, "committed": false,
      "errors": [{ "code": "bank-account.not-found", "message": "No bank account of the company has the IBAN EE231010220000000001.", "field": "iban", "rule": "bank-account-exists" }],
      "contentHash": "sha256:${'c'.repeat(64)}", "preview": null
    }
  ]
}`;

function client(status: number, body: string, headers: Record<string, string> = { 'Content-Type': 'application/json' }) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetch = vi.fn(async (url: string, init: RequestInit) => {
    calls.push({ url, init });
    return new Response(body, { status, headers });
  });
  const api = new HttpApiClient({ baseUrl: '/api', getToken: async () => 'tok', fetch: fetch as unknown as typeof globalThis.fetch });
  return { api, calls };
}

const file = () => new Blob(['<Document/>'], { type: 'application/xml' });

describe('HttpApiClient.uploadBankStatement (BW60, BW64, BW65)', () => {
  it('posts the file as multipart field `file` to /bank/statements?simulate=true with the token and the company', async () => {
    const { api, calls } = client(200, preview);

    await api.uploadBankStatement(file(), 'statement.xml', 'co-7', { simulate: true });

    expect(calls).toHaveLength(1);
    const url = new URL(calls[0]!.url, 'http://localhost');
    expect(url.pathname).toBe('/api/bank/statements');
    expect(url.searchParams.get('simulate')).toBe('true');
    expect(calls[0]!.init.method).toBe('POST');
    const headers = calls[0]!.init.headers as Record<string, string>;
    expect(headers.Authorization).toBe('Bearer tok');
    expect(headers['X-Company-Id']).toBe('co-7');
    // The browser sets the multipart boundary itself; a hand-written Content-Type would lose it.
    expect(Object.keys(headers).map((h) => h.toLowerCase())).not.toContain('content-type');
    const body = calls[0]!.init.body;
    expect(body).toBeInstanceOf(FormData);
    const sent = (body as FormData).get('file');
    expect(sent).toBeInstanceOf(Blob);
    expect((sent as File).name).toBe('statement.xml');
  });

  it('the import itself is the same request without simulate', async () => {
    const { api, calls } = client(200, preview.replace('"simulated": true', '"simulated": false'));

    await api.uploadBankStatement(file(), 'statement.xml', 'co-7', { simulate: false });

    const url = new URL(calls[0]!.url, 'http://localhost');
    expect(url.pathname).toBe('/api/bank/statements');
    expect(url.searchParams.has('simulate')).toBe(false);
  });

  it('keeps every amount exact as decimal text and adapts the statements, previews and errors', async () => {
    // [SCENARIO] BW69
    const { api } = client(200, preview);

    const upload = await api.uploadBankStatement(file(), 'statement.xml', 'co-7', { simulate: true });

    expect(upload.simulated).toBe(true);
    expect(upload.format).toBe('camt.053');
    const [lhv, unknown] = upload.statements;
    expect(lhv!.preview).toMatchObject({ fromDate: '2026-11-05', currency: 'EUR', openingBalance: '100.00', closingBalance: '97.50' });
    expect(lhv!.preview!.lines[0]).toMatchObject({ line: 1, amount: '-2.50', bankReference: 'F1', remittanceText: 'Teenustasu', proposal: null });
    expect(unknown!.bankAccount).toBeNull();
    expect(unknown!.preview).toBeNull();
    expect(unknown!.errors[0]).toMatchObject({ code: 'bank-account.not-found', field: 'iban' });
  });

  it('a 400 bank-file.unreadable rejects with StatementUploadError carrying the status and the typed errors', async () => {
    // [SCENARIO] BW68
    const { api } = client(400, JSON.stringify({ errors: [{ code: 'bank-file.unreadable', message: 'camt.053: not XML.', field: 'file', rule: 'bank-file-readable' }] }));

    const failure = api.uploadBankStatement(file(), 'x.pdf', 'co-7', { simulate: true });

    await expect(failure).rejects.toBeInstanceOf(StatementUploadError);
    await expect(failure).rejects.toMatchObject({ status: 400, errors: [{ code: 'bank-file.unreadable', message: 'camt.053: not XML.' }] });
  });
});

describe('HttpApiClient.download (BW51)', () => {
  it('GETs the route with the token and the company and names the file from Content-Disposition', async () => {
    const { api, calls } = client(200, '<Document/>', { 'Content-Type': 'application/xml', 'Content-Disposition': 'attachment; filename="6f1e00000000400080000000000000d1.xml"' });

    const downloaded = await api.download('/bank/payment-files/f-1', 'co-7');

    expect(new URL(calls[0]!.url, 'http://localhost').pathname).toBe('/api/bank/payment-files/f-1');
    expect(calls[0]!.init.method ?? 'GET').toBe('GET');
    const headers = calls[0]!.init.headers as Record<string, string>;
    expect(headers['X-Company-Id']).toBe('co-7');
    expect(headers.Authorization).toBe('Bearer tok');
    expect(downloaded.fileName).toBe('6f1e00000000400080000000000000d1.xml');
    expect(await downloaded.blob.text()).toBe('<Document/>');
  });

  it('a cancelled file (409) rejects with its status', async () => {
    const { api } = client(409, JSON.stringify({ errors: [{ code: 'payment-file.cancelled', message: 'Cancelled.' }] }));

    await expect(api.download('/bank/payment-files/f-3', 'co-7')).rejects.toBeInstanceOf(ApiError);
    await expect(api.download('/bank/payment-files/f-3', 'co-7')).rejects.toMatchObject({ status: 409 });
  });
});

describe('fileNameFromDisposition', () => {
  it('reads a quoted name, an RFC 5987 name (preferred) and nothing', () => {
    expect(fileNameFromDisposition('attachment; filename="F-1.xml"')).toBe('F-1.xml');
    expect(fileNameFromDisposition("attachment; filename=\"x.xml\"; filename*=UTF-8''Makse%20%C3%B5.xml")).toBe('Makse õ.xml');
    expect(fileNameFromDisposition('attachment')).toBeNull();
    expect(fileNameFromDisposition(null)).toBeNull();
  });
});
